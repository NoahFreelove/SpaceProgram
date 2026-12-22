using System;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

// Impacts, from the size of the crater and the time since it was dug.
internal sealed partial class WorldEventVisuals
{
    private const double CloudLife = 1500;

    /// <summary>How long after a strike there is still something in the air to draw.</summary>
    internal static double BurstLife(double craterRadius, double gravity, bool air) => air ? CloudLife : 1.5 * EjectaSpeed(craterRadius, gravity, false) / gravity;
    internal static double EjectaSpeed(double craterRadius, double gravity, bool air) => Math.Sqrt(gravity * craterRadius * (air ? 6 : 12));

    internal static Burst BurstAt(in Vec3d position, in Vec3d up, in Vec3d along, double craterRadius, double gravity, double airDensity,
        double seconds, Vector3 tint, float seed)
    {
        bool air = airDensity > 0;
        double energy = EventPhysics.ImpactEnergy(craterRadius, gravity), full = air ? EventPhysics.FireballRadius(energy)
            : 0, speed = EjectaSpeed(craterRadius, gravity, air);
        if (!air) return new(position, up, along, seconds, craterRadius, 0, 0, craterRadius, 0, 0, 0, 1, speed, gravity, false, tint, seed);
        double fireball = full * (.25 + .75 * (1 - Math.Exp(-seconds * 900 / full))), top = EventPhysics.CloudTop(energy),
            rise = Math.Max(20, top / 220), risen = 1 - Math.Exp(-seconds / rise), height = .45 * fireball + (top - .45 * full) * risen;
        double cap = fireball * .95 + top * .30 * Math.Pow(risen, 1.2) + 5 * Math.Max(0, seconds - 2 * rise),
            shock = EventPhysics.ShockRadius(energy, airDensity, seconds), fade = Math.Clamp(1 - (shock - full) / (full * 8), 0, 1);
        float kelvin = (float)(500 + 6800 / Math.Pow(1 + seconds * 700 / full, .62)),
            dust = (float)(Smooth(seconds / 1.2) * (1 - Smooth((seconds - .3 * CloudLife) / (.7 * CloudLife))));
        return new(position, up, along, seconds, fireball, height, cap, craterRadius, shock, (float)(fade * fade * Smooth((shock - full * .9) / full)),
            kelvin, dust, speed, gravity, true, tint, seed);
    }

    internal static Scar ScarAt(in Vec3d position, in Vec3d up, in Vec3d along, double craterRadius, double gravity, bool air, double seconds, float seed)
    {
        double flight = 2 * EjectaSpeed(craterRadius, gravity, air) / gravity * .72, landed = Math.Clamp(seconds / flight, 0, 1);
        return new(position, up, along, craterRadius, (float)EventPhysics.CoolingMelt(seconds), (float)Smooth(landed * 3),
            (float)(1 + 9 * landed * landed), (float)(.35 + .65 * Math.Exp(-seconds / 2.0e6)), seed);
    }

    private static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    // ---- the way down ------------------------------------------------------

    private const int TrailBeads = 110; private const double TrailLife = 1100;
    private readonly TrailPoint[] _beads = new TrailPoint[TrailBeads];

    /// <summary>0..1: how fiercely air of this density burns something at this speed.</summary>
    internal static double Ablation(double density, double speed) => Smooth((Math.Log10(Math.Max(1e-30, density) * speed * speed * speed) - 5.8) / 3.4);

    /// <summary>When and how strongly a rock flares as it sheds pieces. Fixed by the rock, not by when it is watched.</summary>
    private static (double Fraction, double Strength) Flare(Strike s, int i)
        => ((i == 0 ? .52 : i == 1 ? .74 : .88) + .06 * Math.Sin(s.Seed * 40 + i * 2.1), .6 + .4 * Math.Cos(s.Seed * 90 + i));

    private void DrawStrike(Strike s, double now, bool map)
    {
        var renderer = services.Renderer; var air = s.Body.Atmosphere; double density = air?.SeaLevelDensity ?? 0;
        if (now < s.Landing && now > s.Landing - Foreshadow) DrawRockOf(s, now);
        if (map) return;
        double entry = air is null ? double.PositiveInfinity : EntryTime(s, air.Value.TopAltitude);
        if (now > entry && now < s.Landing + TrailLife) DrawTrailOf(s, entry, now);
        if (now < s.Landing) return;
        double age = now - s.Landing; Vec3d ground = s.Ground(now), up = s.Turned(s.Site, now), along = s.Turned(s.Along, now);
        renderer.DrawScar(ScarAt(ground, up, along, s.CraterRadius, s.Gravity, air is not null, age, s.Seed));
        if (age > BurstLife(s.CraterRadius, s.Gravity, air is not null)) return;
        var tint = air is null ? new Vector3(.34f, .33f, .32f) : new Vector3(.21f, .165f, .13f);
        var burst = BurstAt(ground, up, along, s.CraterRadius, s.Gravity, density, age, tint, s.Seed); renderer.DrawBurst(burst);
        if (air is null)
        {
            // Nothing holds the vapour together: one white wink, over before it is understood.
            double full = s.CraterRadius; float flash = (float)Math.Exp(-age / .22);
            if (flash > .003f) renderer.DrawSprite(new(ground + up * (full * .6), (float)full * 9, new Vector4(1, .95f, .86f, 1) * flash, 90 * flash, 0,
                SpriteShape.Flare), SpriteBlend.Additive);
            if (flash > .001f) renderer.DrawGlare(ground + up * (full * 1.8), new Vector3(1, .93f, .84f) * (40 * flash), (float)(full * 55)); return;
        }
        DrawFlashOf(s, burst, age, ground, up);
    }

    /// <summary>The light of a strike in air: on the ground and craft around the observer, and in the air between.</summary>
    private void DrawFlashOf(Strike s, in Burst burst, double age, in Vec3d ground, in Vec3d up)
    {
        var renderer = services.Renderer; double full = burst.FireballRadius, reach = full * 118;
        double flash = 30 * EventPhysics.ThermalPulse(s.Energy, age) * services.Settings.BrightFlashes;
        double shine = flash + 5 * Math.Pow(burst.Kelvin / 4000.0, 2.6) * Math.Exp(-age / 25); if (shine < .004) return;
        // White at first, then the colours of a fire going out.
        float cool = (float)Smooth(age / (6 * EventPhysics.BrightestAt(s.Energy))); var color = Vector3.Lerp(new(1, .93f, .82f), new(1, .52f, .20f), cool);
        // The air for tens of kilometres around shines with it, so the light comes from higher up than the fire is.
        Vec3d light = ground + up * (full * 2.4 + burst.CloudHeight + (ground - _eye).Length * .06); renderer.DrawGlare(light, color * (float)shine, (float)reach);
        // Air scatters blue best; redder light than the fire's own keeps the glow around an old one from turning green.
        if (flash > .01) renderer.DrawFlash(ground + up * (full * .3 + burst.CloudHeight), color * Vector3.Lerp(Vector3.One, new(1, .72f, .5f), cool)
            * (float)(flash * reach * reach / 25e6 * .22), full);
        // What the lit sky gives back falls from all sides, on faces turned away as well.
        Vec3d over = _eye - s.Body.AbsolutePosition(s.Landing + age); double near = Math.Exp(-(over.Length - s.Body.Radius) / 9000);
        double here = shine * near * .05 * reach * reach / (reach * reach + 25 * (light - _eye).LengthSquared);
        if (near > .01) renderer.AddLight(_eye + over.Normalized() * 60000, color * (float)here, 1e6f);
    }

    /// <summary>Moment the rock came through the top of the air.</summary>
    private static double EntryTime(Strike s, double topAltitude)
    {
        double low = s.Landing - 400, high = s.Landing;
        for (int i = 0; i < 26; i++) { double mid = (low + high) / 2;
            if (OrbitalMechanics.ToStateVectors(s.Path, mid).Position.Length - s.Body.Radius > topAltitude) low = mid; else high = mid; }
        return high;
    }

    private void DrawTrailOf(Strike s, double entry, double now)
    {
        var air = s.Body.Atmosphere!.Value; double end = Math.Min(now, s.Landing), size = Math.Sqrt(s.RockRadius / 56), drawn = 0;
        Vec3d centre = s.Body.AbsolutePosition(now), before = default;
        for (int i = 0; i < TrailBeads; i++)
        {
            // Beads crowd towards the head, where a few hundred metres matter; the clock of each is fixed enough not to crawl.
            double x = (double)i / (TrailBeads - 1), t = end - (end - entry) * Math.Pow(1 - x, 1.8), age = now - t;
            var state = OrbitalMechanics.ToStateVectors(s.Path, t);
            double altitude = state.Position.Length - s.Body.Radius;
            Vec3d fixed_ = s.Body.Rotation?.ToBodyFixed(state.Position, t) ?? state.Position, place = fixed_
                + FlightEffects.Wind(fixed_, altitude) * (2.2 * age);
            double burn = Ablation(air.DensityAt(altitude), s.Speed), flare = 0;
            for (int k = 0; k < 3; k++) { var (at, strength) = Flare(s, k); double off = ((t - entry) / (s.Landing - entry) - at) / .012;
                flare += strength * Math.Exp(-off * off); }
            double young = Math.Exp(-age / .35), along = (fixed_ - s.Site * s.Body.Radius).Length, swell = .72
                + .28 * Math.Sin(along / 2300 + s.Seed * 9) + .22 * Math.Sin(along / 870),
                radius = size * (60 + 90 * burn + 260 * flare + 19 * Math.Pow(age, .78) * swell) * (1 - .55 * young);
            // Eddies push the train about as it ages; the layers of the wind have already bent it.
            Vec3d high = fixed_.Normalized(), across = Vec3d.Cross(high, Vec3d.UnitY).Normalized();
            place += (across * (Math.Sin(along / 3100) + .5 * Math.Sin(along / 1270 + 2))
                + high * (Math.Sin(along / 2600 + 1) * .7)) * (1500 * Smooth(age / 260));
            if (i > 0) drawn += (fixed_ - before).Length; before = fixed_;
            _beads[i] = new(centre + (s.Body.Rotation?.ToParentRelative(place, now) ?? place), (float)radius,
                (float)((2.4 * burn + 1.6 * flare) * Math.Exp(-age / 420) * Math.Sqrt(60 / (60
                + 9 * Math.Pow(age, .78))) * Smooth((TrailLife - age) / 300) * Smooth(age / .12 + .25)),
                (float)(burn < .02 ? 0 : (3300 + 900 * flare) * Math.Pow(burn, .15) / Math.Pow(1 + age * 1.1, .62)), (float)Smooth(age / 90), along);
        }
        services.Renderer.DrawTrail(_beads, new(.62f, .58f, .54f));
        if (now < s.Landing) DrawHead(s, entry, now);
    }

    private void DrawHead(Strike s, double entry, double now)
    {
        var renderer = services.Renderer; var state = OrbitalMechanics.ToStateVectors(s.Path, now);
        double altitude = state.Position.Length - s.Body.Radius, burn = Ablation(s.Body.Atmosphere!.Value.DensityAt(altitude), s.Speed);
        if (burn <= 0) return;
        Vec3d head = s.Body.AbsolutePosition(now) + state.Position,
            air = state.Velocity - (s.Body.Rotation?.SurfaceVelocityAt(state.Position) ?? Vec3d.Zero), ahead = air.Normalized(),
            side = Vec3d.Cross(ahead, state.Position).Normalized(), other = Vec3d.Cross(ahead, side);
        double part = (now - entry) / (s.Landing - entry), flare = 0, size = Math.Sqrt(s.RockRadius / 56); int seed = (int)(s.Seed * 1000);
        for (int k = 0; k < 3; k++)
        {
            var (at, strength) = Flare(s, k); double broke = entry + at * (s.Landing - entry), since = now - broke; double off = (part - at) / .012;
            flare += strength * Math.Exp(-off * off); if (since is < 0 or > 4.5) continue;
            // Pieces let go at a flare fall behind and burn out one by one.
            for (int j = 0; j < 9; j++)
            {
                double u = Hash(seed + k * 31 + j), v = Hash(seed + k * 57 + j * 3 + 500), life = 1.2 + 3.2 * Hash(seed + j * 7 + k), left = 1 - since / life;
                if (left <= 0) continue;
                double drag = 90 * (.5 + u) * since * since, turn = u * 2 * Math.PI, wide = (60 + 260 * v) * since;
                Vec3d at2 = head - ahead * drag + (side * Math.Cos(turn) + other * Math.Sin(turn)) * wide;
                renderer.DrawStreak(at2, at2 - ahead * (500 + 900 * v) * left, (float)(16 * size), new Vector4(1, .62f, .28f, 1) * (float)(7 * left * burn));
            }
        }
        float shine = (float)(burn * (1 + 2.2 * flare)); double flicker = .92 + .08 * Math.Sin(now * 47) * Math.Sin(now * 31);
        renderer.DrawSprite(new(head, (float)(130 * size * (1 + flare)), new Vector4(1, .93f, .80f, 1) * (float)(38 * shine * flicker), 1.6f, 0,
            SpriteShape.Soft), SpriteBlend.Additive);
        renderer.DrawSprite(new(head, (float)(2600 * size), new Vector4(1, .80f, .55f, 1) * (float)(.55 * shine * flicker), 34 * shine, 0,
            SpriteShape.Flare), SpriteBlend.Additive);
        renderer.DrawGlare(head, new Vector3(1, .80f, .58f) * (float)(1.5 * shine * flicker), (float)(170000 * size));
    }

    // ---- before it arrives -------------------------------------------------

    /// <summary>How long before it lands a rock can first be made out as a point of light.</summary>
    internal const double Foreshadow = 3.2 * 21600;

    /// <summary>Brightness of an approaching rock against the stars. It brightens as the inverse square,
    /// softened so that it is there for days and not only for the last minutes.</summary>
    internal static double ApproachBrightness(double rockRadius, double distance, double untilLanding)
        => Math.Min(9, .75 * Math.Pow(rockRadius / 56, .5) * Math.Pow(1.2e8 / Math.Max(1e5, distance), .62)) * Smooth((Foreshadow - untilLanding) / 30000);

    private void DrawRockOf(Strike s, double now)
    {
        var state = OrbitalMechanics.ToStateVectors(s.Path, now); Vec3d at = s.Body.AbsolutePosition(now) + state.Position; double distance = (at - _eye).Length;
        services.Renderer.DrawRock(new(at, QuatD.FromAxisAngle(new Vec3d(.3, .9, s.Seed).Normalized(), now * .21), s.RockRadius, s.Seed));
        // In the planet's shadow only what the air bends around the limb still reaches it, as in an eclipse of a moon.
        Vec3d toSun = (_sun - at).Normalized(), centre = s.Body.AbsolutePosition(now) - at;
        double along = Vec3d.Dot(centre, toSun), lit = along > 0 && (centre - toSun * along).Length < s.Body.Radius ? .35 : 1;
        double glint = lit * ApproachBrightness(s.RockRadius, distance, s.Landing - now) * (.9 + .1 * Math.Sin(now * .21));
        float seen = (float)Math.Max(s.RockRadius, distance * .0008); // sized by angle: the renderer drops sprites far below a pixel
        if (glint > .01) services.Renderer.DrawSprite(new(at, seen, new Vector4(1, .95f, .88f, 1) * (float)glint, 2.6f, 0, SpriteShape.Soft), SpriteBlend.Additive);
        if (glint > .8) services.Renderer.DrawSprite(new(at, seen, new Vector4(1, .93f, .84f, 1) * (float)(glint * .07), (float)(8 + 2.2 * glint), 0,
            SpriteShape.Flare), SpriteBlend.Additive);
    }

    // ---- meteors -----------------------------------------------------------

    /// <summary>Meteors a second in one place's sky: a few each night, and showers while a swarm is about.</summary>
    internal static double MeteorRate(double daysToSwarm) => .05 + 4.5 * Math.Exp(-daysToSwarm * daysToSwarm / 1.4);

    private const int MeteorSlots = 6;

    private void DrawMeteors(double now)
    {
        CelestialBody? home = null; double nearest = double.MaxValue;
        foreach (var b in _chronicle.Bodies) if (b.Atmosphere is not null) {
            double h = (_eye - b.AbsolutePosition(now)).Length - b.Radius; if (h < b.Radius * .6 && h < nearest) { nearest = h; home = b; } }
        if (home?.Atmosphere is not { } air) return;
        Vec3d centre = home.AbsolutePosition(now), up = (_eye - centre).Normalized(), sun = (_sun - centre).Normalized();
        // Twilight hides all but the best of them.
        double dark = Smooth((-.09 - Vec3d.Dot(up, sun)) / .16); if (dark < .02) return;
        double days = 99; Vec3d radiant = Vec3d.Zero;
        foreach (var s in _chronicle.Strikes) if (s.Mass > 1e8 && Math.Abs(s.Landing - now) / 21600 is var d && d < days) {
            days = d; radiant = OrbitalMechanics.ToStateVectors(s.Path, s.Spawned).Velocity.Normalized(); }
        double rate = MeteorRate(days); long second = (long)Math.Floor(now);
        for (long k = second - 1; k <= second; k++) for (int j = 0; j < MeteorSlots; j++)
        {
            // Each slot of a second either holds a meteor or does not, whoever asks and whenever.
            int key = unchecked((int)(k * 7349 + j * 911)); if (Hash(key) * MeteorSlots > rate) continue;
            double born = k + Hash(key + 1), life = .35 + .9 * Hash(key + 2), x = (now - born) / life; if (x is < 0 or > 1.35) continue;
            Vec3d side = Vec3d.Cross(up, Math.Abs(up.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized(), other = Vec3d.Cross(up, side);
            double turn = Hash(key + 3) * 2 * Math.PI, away = 15000 + 170000 * Math.Sqrt(Hash(key + 4));
            double top = home.Radius + air.ScaleHeight * (9.5 + 2 * Hash(key + 5));
            Vec3d start = ((up * home.Radius) + (side * Math.Cos(turn) + other * Math.Sin(turn)) * away).Normalized() * top, aim = days < 3
                && Hash(key + 6) < .85 ? radiant : (side * Math.Cos(turn * 7) + other * Math.Sin(turn * 7) - up * .7).Normalized();
            if (Vec3d.Dot(aim, start) > 0) aim -= start.Normalized() * (Vec3d.Dot(aim, start.Normalized()) * 1.4);
            double speed = 24000 + 16000 * Hash(key + 7), bright = (1.3 + 9 * Math.Pow(Hash(key + 8), 6)) * dark, glow = Math.Sin(Math.PI * Math.Min(1, x)) * bright;
            Vec3d At(double part) => centre + start + aim * (speed * Math.Max(0, part) * life);
            // The train dims and narrows behind the head; one even line would read as a scratch on the picture.
            double front = Math.Min(x, 1);
            for (int i = 0; i < TrainPieces; i++)
            {
                double near = front - Train * i / TrainPieces, far = front - Train * (i + 1) / TrainPieces; if (near <= 0) break;
                double left = MeteorTrain((i + .5) / TrainPieces);
                services.Renderer.DrawStreak(At(near), At(far), (float)(14 + 34 * left), new Vector4(.74f, .90f, 1, 1) * (float)(glow * 1.5 * left));
            }
            if (x < 1) services.Renderer.DrawSprite(new(At(x), 70, new Vector4(1, .97f, .90f, 1) * (float)(glow * 2.2), 1.7f, 0, SpriteShape.Soft),
                SpriteBlend.Additive);
        }
    }

    private const int TrainPieces = 9; private const double Train = .8;
    /// <summary>Brightness of a meteor's train from its head (0) to its end (1).</summary>
    internal static double MeteorTrain(double behind) => Math.Pow(1 - Math.Clamp(behind, 0, 1), 2.6);

    private static double Hash(int n) { uint h = unchecked((uint)n * 2654435769u); h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; h *= 3266489917u;
        h ^= h >> 16; return h / 4294967296.0; }
}
