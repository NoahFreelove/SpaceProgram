using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using Engine.Core;

namespace Engine.Sim;

/// <summary>A collision of two worlds that has happened. Kept with the world for good, so that whoever looks later can tell why it looks as it does.</summary>
/// <param name="Around">The body the two went round together; what got away of them goes round it now. If they were too fast for that, the one further in.</param>
/// <param name="Site">Where the larger world was struck, unit vector fixed to its ground as it is afterwards.</param>
/// <param name="FarSite">The same for the smaller one, where that is still there.</param>
/// <param name="Normal">From the middle of the larger world to that of the smaller, in the frame of the root.</param>
/// <param name="Motion">Velocity of the smaller world as the larger one saw it, m/s, in the same frame.</param>
/// <param name="Energy">Energy of motion that went in, J.</param>
/// <param name="Heat">What of it, and of the fall together, was left as heat, J.</param>
/// <param name="NewGround">Whether the larger world melted all over and has another surface now.</param>
/// <param name="FarNewGround">The same for the smaller one.</param>
public sealed record WorldCollision(long Tick, [property: JsonConverter(typeof(JsonStringEnumConverter<CollisionKind>))] CollisionKind Kind, string Larger, string Smaller, string Around,
    double[] Site, double[] FarSite, double[] Normal, double[] Motion, double ImpactParameter, double Energy, double Heat, double RingKg, double LostKg,
    double OldRadius, double OldFarRadius, double NewRadius, double CraterRadius, bool NewGround, bool FarNewGround)
{
    [JsonIgnore] public bool LargerIsGone => Kind == CollisionKind.Shattered;
    [JsonIgnore] public bool SmallerIsGone => Kind != CollisionKind.HitAndRun;
    public bool Involves(string body) => Larger == body || Smaller == body;
}

/// <summary>Two worlds that are going to touch.</summary>
/// <param name="Speed">Of one as seen from the other when they do, m/s.</param>
public readonly record struct ComingCollision(CelestialBody Larger, CelestialBody Smaller, double TimeSeconds, double Speed);

/// <param name="OnTheGround">Who stood on one of the two when it happened, with the name of the world. They are where the world put them; what that means for a craft is for the game to say.</param>
public readonly record struct WorldsCollidedEventArgs(WorldCollision Collision, IReadOnlyList<(Vessel Vessel, string World)> OnTheGround);

/// <summary>What two worlds that touch do to each other. The laws are in <see cref="GiantImpact"/>, the numbers behind this in PRECISION.md §91.</summary>
public sealed partial class BodyStateController
{
    /// <summary>Raised after two worlds have collided and everything is in its new place.</summary>
    public event Action<WorldsCollidedEventArgs>? WorldsCollided;
    /// <summary>Every collision so far, the oldest first.</summary>
    public IReadOnlyList<WorldCollision> Collisions => _collisions;
    private readonly List<WorldCollision> _collisions = [];
    private const int MostCollisions = 64;

    /// <summary>Pieces a collision throws out unless somebody asks for another number.</summary>
    public const int CollisionDebris = 640;
    /// <summary>Rock melted per square metre, on the average over a whole world, above which nothing of its old surface is left: a hundred metres deep, J/m².</summary>
    public const double MeltEnergy = 100 * 3000 * 1.5e6;
    /// <summary>No world spins faster than this part of the speed at which its equator would come off.</summary>
    private const double FastestSpin = .5;

    internal sealed record CollisionPlan(WorldCollision Record, List<(Vessel, string)> OnTheGround, CelestialBody[]? Parting, double PartingSeconds, (CelestialBody Body, OrbitalElements Orbit)[] Before, List<(CelestialBody Body, QuatD Turn)> Turned);

    /// <summary>Works out what a contact does, and stages all of it. Nothing is changed yet.</summary>
    internal CollisionPlan StageCollision(BodyTransaction tx, in BodyImpactEventArgs hit, ulong seed, int pieces)
    {
        double time = _clock.CurrentSeconds; const double g = DisruptionPlanner.GravitationalConstant; bool first = hit.BodyA.GravitationalParameter >= hit.BodyB.GravitationalParameter;
        CelestialBody large = first ? hit.BodyA : hit.BodyB, small = first ? hit.BodyB : hit.BodyA; OrbitalState one = first ? hit.StateA : hit.StateB, two = first ? hit.StateB : hit.StateA;
        if (large.Parent is null || ReferenceEquals(large.Parent, small)) throw new InvalidOperationException($"collision-refused: {small.Name} and {large.Name} are not two worlds that can become one.");
        CelestialBody around = large.Parent; OrbitalState centre = around.AbsoluteState(time); double room = Sphere(around, around.GravitationalParameter, around.ParentRelativeState(time), time);
        double m1 = large.GravitationalParameter / g, m2 = small.GravitationalParameter / g, total = m1 + m2; Vec3d apart = two.Position - one.Position, motion = two.Velocity - one.Velocity;
        double distance = apart.Length, speed = Math.Max(1e-3, motion.Length); Vec3d normal = apart / distance, course = motion / speed;
        double b = Math.Clamp(Vec3d.Cross(normal, course).Length, 0, 1); bool hole = large.Radius < 1e-3 * small.Radius;
        var o = GiantImpact.Judge(m1, large.Radius, m2, small.Radius, speed, b);
        if (hole) o = new(CollisionKind.Merger, total, 0, 0, 0, o.EscapeSpeed, o.Energy);
        // A world too light to hold on to anybody who walks about on it is no world, and goes with the rest.
        if (o.SecondKg > 0 && !Holding(small, o.SecondKg / m2)) o = o with { Kind = CollisionKind.Erosion, SecondKg = 0, LostKg = o.LostKg + o.SecondKg };
        if (o.LargestKg > 0 && !Holding(large, o.LargestKg / m1)) o = o with { Kind = CollisionKind.Shattered, LargestKg = 0, RingKg = 0, SecondKg = 0, LostKg = total };
        Vec3d middle = (one.Position * m1 + two.Position * m2) / total, drift = (one.Velocity * m1 + two.Velocity * m2) / total, spinning = Vec3d.Cross(apart, motion) * (m1 * m2 / total);
        Vec3d axis = spinning.LengthSquared > 0 ? spinning.Normalized() : large.Rotation?.SpinAxis ?? Vec3d.UnitY; var random = new SplitMix64(seed);

        // Where the pieces that got away go. If there is no room for them round the body in the middle, the larger world keeps them.
        double largest = o.LargestKg, second = o.SecondKg, ring = o.RingKg, lost = o.LostKg; DisruptionPlan? thrown = null, held = null; double thrownEnergy = 0; string going = around.Name;
        double clear = large.Radius + 2 * small.Radius, stone = .004 * large.Radius; pieces = Math.Clamp(pieces, 8, MaxDebrisParticles);
        if (lost > 0)
        {
            double fling = Math.Min(o.EscapeSpeed * .4, speed * .4); int count = ring > 0 ? pieces * 2 / 5 : pieces;
            // A few stones stand for a little rock.
            count = Math.Clamp((int)(count * Math.Sqrt(lost / total / 1e-3)), Math.Min(48, count), count);
            // Too fast for the planet they went round? Then the pieces go round what that goes round.
            for (CelestialBody? round = around; round is not null && thrown is null; round = round.Parent)
            {
                OrbitalState there = round.AbsoluteState(time); double free = ReferenceEquals(round, around) ? room : Sphere(round, round.GravitationalParameter, round.ParentRelativeState(time), time);
                thrown = Fling(round, new(middle - there.Position, drift - there.Velocity), lost, count, free, clear, fling, stone, axis, largest + second + ring > 0 ? Vec3d.Zero : spinning + Spin(large, m1) + Spin(small, m2), ref random, seed, time, out thrownEnergy); if (thrown is not null) going = round.Name;
            }
            if (thrown is null) { if (o.Kind == CollisionKind.Shattered) throw new InvalidOperationException($"collision-refused: there is no way round {around.Name} or anything else for what is left."); largest += lost; lost = 0; }
        }
        double reach = large.Radius * Math.Cbrt((largest + ring) / m1), sphere = 0;
        if (largest > 0)
        {
            sphere = Sphere(large, largest * g, new(middle - centre.Position, drift - centre.Velocity), time);
        }
        if (ring > 0)
        {
            double inner = Math.Max(1.25 * reach, 1.05 * (reach + (large.Atmosphere?.TopAltitude ?? 0) + (large.Terrain?.AmplitudeMeters ?? 0))), outer = Math.Max(2.6 * reach, 1.3 * inner);
            Vec3d plane = (spinning + Spin(large, m1) + Spin(small, m2)) is { LengthSquared: > 0 } whole ? whole.Normalized() : axis;
            if (outer < .8 * sphere) held = Ring(large, largest * g, ring, thrown is null ? pieces : pieces - pieces * 2 / 5, inner, outer, stone, plane, ref random, seed ^ 0x52494E47UL, time);
            else { largest += ring; ring = 0; }
        }

        // The two, or the one, that go on from here: their middle keeps the place and the motion it had.
        Vec3d parting = Vec3d.Zero, leaving = Vec3d.Zero; double left = largest + second, wide = large.Radius * Math.Cbrt(largest / m1), narrow = small.Radius * Math.Cbrt(second / m2), closing = 0;
        if (second > 0)
        {
            // A hair apart, so that they do not touch again at once, on the way they were going and past each other.
            double gap = 1.02 * Math.Max(distance, wide + narrow), pull = 2 * left * g, away = Math.Sqrt(Math.Max(0, o.LeavingSpeed * o.LeavingSpeed - pull / distance + pull / gap));
            Vec3d along = course - normal * Vec3d.Dot(course, normal); along = along.LengthSquared > 0 ? along.Normalized() : Vec3d.Cross(axis, normal);
            double sideways = Math.Min(away, speed * b * distance / gap); leaving = along * sideways + normal * Math.Sqrt(Math.Max(0, away * away - sideways * sideways)); parting = normal * gap;
            closing = Flight(gap, 1.5 * sphere, away * away - pull / gap, pull);
        }
        OrbitalState Settled(double share) => new(middle + parting * share, drift + leaving * share);
        OrbitalState endOne = Settled(left > 0 ? -second / left : 0), endTwo = Settled(left > 0 ? largest / left : 0);

        // Heat is what is missing: motion, and what the two and their pieces had against their own weight.
        double Bound(double mass, double radius) => mass <= 0 ? 0 : -.6 * g * mass * mass / radius;
        double before = o.Energy + Bound(m1, large.Radius) + Bound(m2, small.Radius) - g * m1 * m2 / distance;
        double after = Bound(largest, wide) + Bound(second, Math.Max(narrow, 1)) + thrownEnergy + (second > 0 ? largest * second / left * leaving.LengthSquared / 2 - g * largest * second / parting.Length : 0)
            - (held is null ? 0 : g * largest * ring / (2 * 1.9 * reach));
        double heat = Math.Max(0, before - after), melting = second > 0 ? heat / 2 : heat;
        bool Melts(CelestialBody body) => body.Terrain is not null && melting > MeltEnergy * 4 * Math.PI * body.Radius * body.Radius;
        bool newOne = largest > 0 && (Melts(large) || large.Terrain is not null && largest < .9 * m1), newTwo = second > 0 && (Melts(small) || small.Terrain is not null && second < .98 * m2);

        var standing = _vessels.Vessels.Where(v => v.Mode == VesselMode.Landed && (ReferenceEquals(v.Parent, large) || ReferenceEquals(v.Parent, small))).Select(v => (v, v.Parent.Name)).ToList();
        Vec3d site = Fixed(large, normal), farSite = Fixed(small, -normal); double dug = 0;
        // Whatever turned about the middle before still does: in the ring, in the way the two part, and for the rest in how they spin. Each keeps its own and takes its part of what is over.
        var turned = new List<(CelestialBody, QuatD)>(); double across1 = newOne ? wide : large.Radius, across2 = newTwo ? narrow : small.Radius, load = largest * across1 * across1, extra = second * across2 * across2;
        Vec3d over = spinning + Spin(large, m1) + Spin(small, m2) - (held is null ? Vec3d.Zero : Turning(held, time)) - (second > 0 ? Vec3d.Cross(parting, leaving) * (largest * second / left) : Vec3d.Zero);
        Vec3d Share(CelestialBody body, double mass, double part) => second > 0 ? Spin(body, mass) + (over - Spin(large, m1) - Spin(small, m2)) * (part / (load + extra)) : over;
        if (largest > 0)
        {
            Stage(large, largest, wide, endOne, newOne, Share(large, m1, load), seed);
            if (!newOne && large.Terrain is { } ground)
            {
                var crater = CraterScaling.FromImpact(site, m2, speed, large.GravitationalParameter / (large.Radius * large.Radius)); double depth = Math.Min(crater.DepthMeters, .03 * large.Radius);
                // Something as big as this does not dig a bowl but a basin: wide, and shallow for its width.
                if (CraterValidation.ClampToBounds(crater with { RadiusMeters = Math.Min(crater.RadiusMeters, 1.2 * large.Radius), DepthMeters = depth, RimHeightMeters = depth / 4 }, large.Radius, large.PhysicsAltitude, ground.AmplitudeMeters) is { } basin)
                { tx.AddCrater(large, basin); dug = basin.RadiusMeters; }
            }
            if (held is not null) tx.SpawnDebrisFromPlan(held);
        }
        else Drop(large);
        if (second > 0) Stage(small, second, narrow, endTwo, newTwo, Share(small, m2, extra), seed + 1); else Drop(small);
        if (thrown is not null) tx.SpawnDebrisFromPlan(thrown);

        // Two that part, and one that is left on its way down or out, go on in a window of their own until they are somewhere.
        CelestialBody[]? onward = second > 0 ? [large, small] : null; if (second > 0) { tx.Loosen(large); tx.Loosen(small); }
        else if (largest > 0 && around.Parent is not null && !Holds(around, around.GravitationalParameter, around.Radius, room, centre, large, endOne))
        {
            Vec3d out1 = endOne.Position - centre.Position, moving = endOne.Velocity - centre.Velocity; double pull = 2 * (around.GravitationalParameter + largest * g), energy = moving.LengthSquared - pull / out1.Length, span = -pull / (2 * energy);
            onward = [around, large]; tx.Loosen(large); closing = energy < 0 && 2 * span < room ? Math.Clamp(2.2 * Math.PI * Math.Sqrt(2 * span * span * span / pull), 600, 1e8) : 2 * Flight(out1.Length, 1.2 * room, Math.Max(energy, 0), pull);
        }

        var record = new WorldCollision(_clock.TickCount, o.Kind, large.Name, small.Name, going, Numbers(site), Numbers(farSite), Numbers(normal), Numbers(motion), b, o.Energy, heat, ring, lost,
            large.Radius, small.Radius, largest > 0 ? newOne ? wide : large.Radius : 0, dug, newOne, newTwo);
        return new(record, standing, onward, closing, onward is null ? [] : [.. onward.Select(b => (b, b.Orbit!.Value))], turned);

        Vec3d Fixed(CelestialBody body, in Vec3d direction) => (body.Rotation?.ToBodyFixed(direction, time) ?? direction).Normalized();
        static Vec3d Spin(CelestialBody body, double mass) => (body.Rotation?.AngularVelocity ?? Vec3d.Zero) * (.4 * mass * body.Radius * body.Radius);
        void Stage(CelestialBody body, double mass, double radius, in OrbitalState state, bool melted, in Vec3d turning, ulong ground)
        {
            tx.SetMass(body, mass * g); CelestialBody parent = ReferenceEquals(body.Parent, large) && !ReferenceEquals(body, large) ? large : body.Parent!;
            OrbitalState frame = ReferenceEquals(parent, large) ? endOne : parent.AbsoluteState(time); tx.SetState(body, new(state.Position - frame.Position, state.Velocity - frame.Velocity));
            if (!melted) radius = body.Radius; Vec3d rate = turning / (.4 * mass * radius * radius); double fastest = FastestSpin * Math.Sqrt(mass * g / (radius * radius * radius)); if (rate.Length > fastest) rate *= fastest / rate.Length;
            if (!melted)
            {
                // Ground that stays keeps its poles, and with them every place that has a name. Its days get longer or shorter.
                if (body.Rotation is not { } kept || Vec3d.Dot(rate, kept.SpinAxis) is var pace && (Math.Abs(pace) < 1e-9 || Math.Abs(pace - 2 * Math.PI / kept.SiderealPeriodSeconds) < 1e-12)) return;
                tx.Reshape(body, body.Shape with { Rotation = new BodyRotation(2 * Math.PI / pace, kept.AngleAt(time) % (2 * Math.PI), kept.SpinAxis, time) }); return;
            }
            // Its axis may point elsewhere now. The new ground starts out as nearly as it was lying as that allows, and what is left of the difference goes to whoever stands on it.
            BodyRotation? spin = body.Rotation;
            if (rate.Length >= 1e-9)
            {
                Vec3d pole = rate.Normalized(); QuatD was = body.Rotation?.OrientationAt(time) ?? QuatD.Identity, twist = was * QuatD.FromToRotation(Vec3d.UnitY, pole).Conjugate();
                var next = new BodyRotation(2 * Math.PI / rate.Length, 2 * Math.Atan2(Vec3d.Dot(new(twist.X, twist.Y, twist.Z), pole), twist.W), pole, time); spin = next;
                QuatD turn = next.OrientationAt(time).Conjugate() * was; turned.Add((body, turn)); if (ReferenceEquals(body, large)) site = turn.Rotate(site).Normalized(); else farSite = turn.Rotate(farSite).Normalized();
            }
            var old = body.Terrain!.Value; double relief = .45 * old.AmplitudeMeters * Math.Min(1, radius / body.Radius); tx.Reshape(body, new(radius, spin, Cooled(old, radius, relief, unchecked((int)(ground ^ ground >> 32)), ReferenceEquals(body, large) ? site : farSite, ReferenceEquals(body, large) ? small.Radius : large.Radius), null, body.Atmosphere is null ? body.PhysicsAltitude * Math.Min(1, radius / body.Radius) : body.PhysicsAltitude, true));
        }
        bool Holding(CelestialBody body, double share)
        {
            if (body.Terrain is null) return true; double size = Math.Cbrt(share), exit = body.Atmosphere is null ? body.PhysicsExitRadius * size : body.PhysicsExitRadius;
            return 1.2 * exit < Sphere(body, body.GravitationalParameter * share, body.ParentRelativeState(time), time);
        }
        void Drop(CelestialBody body)
        {
            foreach (var field in _debrisFields) if (ReferenceEquals(field.Parent, body)) tx.RemoveDebrisField(field);
            foreach (var moon in body.Children.ToArray())
            {
                if (ReferenceEquals(moon, large) || ReferenceEquals(moon, small)) continue; OrbitalState state = moon.AbsoluteState(time);
                if (largest > 0 && Holds(large, largest * g, wide, sphere, endOne, moon, state)) tx.Adopt(moon, large, new(state.Position - endOne.Position, state.Velocity - endOne.Velocity));
                else if (Holds(around, around.GravitationalParameter, around.Radius, room, centre, moon, state))
                {
                    // It flies past the survivor too fast to stay, so whose sphere it is in just now does not count.
                    tx.Adopt(moon, around, new(state.Position - centre.Position, state.Velocity - centre.Velocity)); tx.Loosen(moon);
                }
                else Drop(moon);
            }
            tx.RemoveBody(body);
        }
        bool Holds(CelestialBody by, double mu, double radius, double space, in OrbitalState at, CelestialBody moon, in OrbitalState state)
        {
            try { var orbit = OrbitalMechanics.FromStateVectors(state.Position - at.Position, state.Velocity - at.Velocity, mu, time); return orbit.Eccentricity < 1 && orbit.PeriapsisRadius > radius + moon.Radius && orbit.ApoapsisRadius < .9 * space; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        }
    }

    /// <summary>Sphere of influence a body has on rails, whatever window it may be in now.</summary>
    private static double Sphere(CelestialBody body, double mu, in OrbitalState relative, double time)
    {
        if (body.Parent is not { } parent) return double.PositiveInfinity;
        try { var orbit = OrbitalMechanics.FromStateVectors(relative.Position, relative.Velocity, parent.GravitationalParameter, time); return CelestialBody.SoiRadiusFor(orbit.SemiMajorAxis, orbit.Eccentricity, mu, parent.GravitationalParameter, parent.Parent is null) is var r && r > 0 ? r : body.SoiRadius; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return body.SoiRadius; }
    }

    /// <summary>How long it takes to get from one distance to another, with a speed left over at the end, s.</summary>
    private static double Flight(double from, double to, double leftOver, double pull)
    {
        double time = 0, rest = Math.Max(1, leftOver); for (double r = from; r < to;) { double step = .05 * r; time += step / Math.Sqrt(rest + pull / (r + step / 2)); r += step; }
        return Math.Clamp(time, 600, 1e7);
    }

    /// <summary>The ground a molten world cools to. The lie of the old one is gone, and with it every plain that somebody had levelled: there are
    /// swells as wide as continents, seas of lava that has set, rifts where the crust was torn, and one great hollow where the other world went under.</summary>
    /// <param name="site">Where that was, fixed to the new ground.</param>
    /// <param name="wide">Radius of what went under or by, m.</param>
    private static TerrainModel Cooled(in TerrainModel old, double radius, double relief, int seed, in Vec3d site, double wide)
    {
        double h = relief, hollow = Math.Clamp(1.1 * wide, .15 * radius, .9 * radius); var plain = new TerrainModel(seed, relief, .45, 7);
        var shaped = plain with
        {
            Shape = new TerrainShape
            {
                ReferenceRadius = radius, Warp = new(.22 * radius, .035 * radius), Continents = new(.75 * radius, 8, [[-1.2, -.42 * h], [-.35, -.24 * h], [0, -.07 * h], [.3, .13 * h], [.7, .30 * h], [1.3, .48 * h]]),
                Landforms = [new(LandformKind.Rise, Numbers(site), 1.5 * hollow, -.12 * h), new(LandformKind.Basin, Numbers(site), hollow, .22 * h)], Flood = new(-.22 * h, 200),
                Cracks = new(.11 * radius, Math.Max(80, .004 * radius), .05 * h, .02 * h, .4), Hills = new(.022 * radius, .06 * h, Math.Max(1, radius * 2.5e-6), .22, .5, 8),
            },
        };
        try { shaped.Validate(); return shaped; } catch (InvalidOperationException) { return plain; }   // too small a world for lengths in metres
    }
    private static double[] Numbers(in Vec3d v) => [v.X, v.Y, v.Z];

    /// <summary>Pieces that leave together with their opposite number, so that the middle of all of them moves as the middle of the two worlds did.</summary>
    /// <param name="turning">What the pieces have to go on turning with, kg m²/s, if there is nothing else left that could.</param>
    private static DisruptionPlan? Fling(CelestialBody around, OrbitalState middle, double mass, int count, double room, double clear, double speed, double stone, in Vec3d axis, Vec3d turning, ref SplitMix64 random, ulong seed, double time, out double energy)
    {
        energy = 0; var flown = new List<(Vec3d Way, double Fast)>(count); double mu = around.GravitationalParameter, floor = 1.02 * around.ClearRadius, roof = double.IsInfinity(room) ? 1e14 : .9 * room; count = count / 2 * 2;
        var orbits = new List<OrbitalElements>(count); var weights = new List<double>(count); double whole = 0; Vec3d across = Vec3d.Cross(Math.Abs(axis.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX, axis).Normalized(), other = Vec3d.Cross(axis, across);
        for (int i = 0; i < count / 2; i++)
        {
            double fit = 1; bool placed = false;
            for (int attempt = 0; attempt < 12 && !placed; attempt++, fit *= .6)
            {
                double angle = random.NextInRange(0, 2 * Math.PI), tilt = random.NextInRange(-1, 1); tilt *= tilt * tilt * .9; Vec3d way = ((across * Math.Cos(angle) + other * Math.Sin(angle)) * Math.Sqrt(1 - tilt * tilt) + axis * tilt).Normalized();
                double far = clear * random.NextInRange(1, 1.8), fast = speed * fit * random.NextInRange(.15, 1), weight = Math.Pow(random.NextInRange(.02, 1), -.6);
                if (Conic(middle.Position + way * far, middle.Velocity + way * fast) is not { } here || Conic(middle.Position - way * far, middle.Velocity - way * fast) is not { } there) continue;
                orbits.Add(here); orbits.Add(there); weights.Add(weight); weights.Add(weight); whole += 2 * weight; energy += weight * fast * fast; flown.Add((way * far, fast)); placed = true;
            }
        }
        if (orbits.Count < 8) return null; energy *= mass / whole; if (turning.LengthSquared > 0 && !Turn(ref energy) && around.Parent is not null) return null; return Plan(around, orbits, weights, whole, mass, stone, axis, seed);

        // All of them together turn about the middle like one body, just so fast that what was turning before still does. How fast a piece flies outwards does not matter for that.
        bool Turn(ref double energy)
        {
            Vec3d a = Vec3d.Zero, b = Vec3d.Zero, c = Vec3d.Zero; double each = 2 * mass / whole; bool all = true;
            for (int i = 0; i < flown.Count; i++) { Vec3d r = flown[i].Way; double m = weights[2 * i] * each, r2 = r.LengthSquared; a += (new Vec3d(r2, 0, 0) - r * r.X) * m; b += (new Vec3d(0, r2, 0) - r * r.Y) * m; c += (new Vec3d(0, 0, r2) - r * r.Z) * m; }
            double whole3 = Vec3d.Dot(a, Vec3d.Cross(b, c)); Vec3d rate = new Vec3d(Vec3d.Dot(turning, Vec3d.Cross(b, c)), Vec3d.Dot(a, Vec3d.Cross(turning, c)), Vec3d.Dot(a, Vec3d.Cross(b, turning))) / whole3; energy = Vec3d.Dot(rate, turning) / 2;
            for (int i = 0; i < flown.Count; i++)
            {
                var (r, fast) = flown[i]; Vec3d way = r.Normalized(), round = Vec3d.Cross(rate, r); bool there = false;
                for (int attempt = 0; attempt < 12 && !there; attempt++, fast *= there ? 1 : .6)
                    if (Conic(middle.Position + r, middle.Velocity + way * fast + round) is { } hither && Conic(middle.Position - r, middle.Velocity - way * fast - round) is { } thither) { orbits[2 * i] = hither; orbits[2 * i + 1] = thither; there = true; }
                all &= there; energy += weights[2 * i] * fast * fast * mass / whole;
            }
            return all;
        }

        OrbitalElements? Conic(in Vec3d position, in Vec3d velocity)
        {
            try { var o = OrbitalMechanics.FromStateVectors(position, velocity, mu, time); return o.Eccentricity < .999 && o.PeriapsisRadius > floor && o.ApoapsisRadius < roof ? o : null; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return null; }
        }
    }

    /// <summary>Pieces that stay: a thick ring round the middle of the world, each with its opposite number again.</summary>
    private static DisruptionPlan Ring(CelestialBody around, double mu, double mass, int count, double inner, double outer, double stone, in Vec3d axis, ref SplitMix64 random, ulong seed, double time)
    {
        count = Math.Max(8, count / 2 * 2); var orbits = new List<OrbitalElements>(count); var weights = new List<double>(count); double whole = 0; Vec3d across = Vec3d.Cross(Math.Abs(axis.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX, axis).Normalized();
        for (int i = 0; i < count / 2; i++)
        {
            double u = random.NextInRange(0, 1), size = inner * 1.08 + (outer - inner * 1.08) * u * Math.Sqrt(u), angle = random.NextInRange(0, 2 * Math.PI), node = random.NextInRange(0, 2 * Math.PI), tilt = .12 * Math.Pow(random.NextInRange(0, 1), 2), weight = Math.Pow(random.NextInRange(.02, 1), -.6);
            double odd = Math.Min(.14 * random.NextInRange(0, 1), Math.Max(0, 1 - inner / size)); Vec3d plane = QuatD.FromAxisAngle(QuatD.FromAxisAngle(axis, node).Rotate(across), tilt).Rotate(axis);
            Vec3d way = QuatD.FromAxisAngle(plane, angle).Rotate(Vec3d.Cross(Math.Abs(plane.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX, plane).Normalized()); double low = size * (1 - odd); Vec3d motion = Vec3d.Cross(plane, way) * Math.Sqrt(mu / size * (1 + odd) / (1 - odd));
            orbits.Add(OrbitalMechanics.FromStateVectors(way * low, motion, mu, time)); orbits.Add(OrbitalMechanics.FromStateVectors(way * -low, motion * -1, mu, time)); weights.Add(weight); weights.Add(weight); whole += 2 * weight;
        }
        return Plan(around, orbits, weights, whole, mass, stone, axis, seed);
    }

    /// <param name="stone">Largest a piece may be, m. Each stands for a cloud of rocks; as one lump of its whole mass it would be wider than the ring.</param>
    private static DisruptionPlan Plan(CelestialBody around, List<OrbitalElements> orbits, List<double> weights, double whole, double mass, double stone, in Vec3d axis, ulong seed)
    {
        var masses = weights.Select(w => w / whole * mass).ToArray(); double size = Math.Min(stone, Math.Cbrt(mass / orbits.Count / (4.0 / 3 * Math.PI * DisruptionPlanner.AssumedDebrisDensity)));
        return new(new DebrisFieldSpec(around, seed, orbits.Count, mass, orbits.Min(o => o.PeriapsisRadius), orbits.Max(o => o.ApoapsisRadius), orbits.Max(o => o.Inclination), size, Math.PI * size * size, around.IsCentre), masses, orbits, mass, axis);
    }

    /// <summary>How much some pieces turn about the middle of the body they go round, kg m²/s.</summary>
    private static Vec3d Turning(DisruptionPlan plan, double time)
    {
        Vec3d sum = Vec3d.Zero; for (int i = 0; i < plan.ParticleOrbits.Count; i++) { var s = OrbitalMechanics.ToStateVectors(plan.ParticleOrbits[i], time); sum += Vec3d.Cross(s.Position, s.Velocity) * plan.ParticleMasses[i]; }
        return sum;
    }

    /// <summary>What is left to do once the staged collision has been committed.</summary>
    internal void FinishCollision(CollisionPlan plan)
    {
        foreach (var (body, turn) in plan.Turned) _vessels.TurnLandedVessels(body, turn);
        _collisions.Add(plan.Record); if (_collisions.Count > MostCollisions) _collisions.RemoveAt(0);
        if (plan.Parting is { } two)
        {
            PromoteToNBody(two, new NBodyWindowOptions(MaxWindowSimSeconds: plan.PartingSeconds, CollideOnContact: true));
            // In a window the window says where a body is. The orbit it is written down with is only kept, and has to be one that a body may have.
            foreach (var (body, orbit) in plan.Before) body.SetOrbitInternal(orbit with { GravitationalParameter = body.Parent!.GravitationalParameter });
        }
        PublishBodyNotification(() => WorldsCollided?.Invoke(new(plan.Record, plan.OnTheGround)));
    }

    private (NBodyWindow Window, AdaptiveNBodySolver Ahead, ComingCollision? Found)? _scout;
    /// <summary>The next two worlds to touch in the window that is open, once they have come into view. Every call looks a little further, up to a
    /// month, so ask once a tick. It is the same reckoning as the one that moves the worlds, so it is right to the tick. Changes nothing.</summary>
    /// <param name="stride">How much further to look this time, s.</param>
    public ComingCollision? NextCollision(double stride = 20000)
    {
        if (_nBodyWindows.Count == 0 || _nBodyWindows[0] is not { ContactReported: false } window) { _scout = null; return null; }
        if (_scout is not { } scout || !ReferenceEquals(scout.Window, window) || scout.Found is null && scout.Ahead.RequestedTick < _clock.TickCount) scout = (window, window.Ahead(), null);
        if (scout.Found is null)
        {
            double dt = _clock.FixedDeltaTime; long furthest = Math.Min(window.DeadlineTick, _clock.TickCount + (long)(2.6e6 / dt)), next = Math.Min(furthest, Math.Max(_clock.TickCount, scout.Ahead.RequestedTick) + (long)(stride / dt));
            try { if (next > scout.Ahead.RequestedTick) scout.Ahead.AdvanceTo(next); } catch (InvalidOperationException) { }   // what cannot be reckoned cannot be foretold
            if (scout.Ahead.FirstContact is { } hit && scout.Ahead.ContactTick is { } tick)
            {
                double[] root = scout.Ahead.RootStateAt(tick); CelestialBody a = window.Bodies[hit.First], b = window.Bodies[hit.Second]; Vec3d motion = AdaptiveNBodySolver.Read(root, hit.First * 6 + 3) - AdaptiveNBodySolver.Read(root, hit.Second * 6 + 3);
                scout.Found = a.GravitationalParameter >= b.GravitationalParameter ? new(a, b, _clock.ToSeconds(new SimTime(tick)), motion.Length) : new(b, a, _clock.ToSeconds(new SimTime(tick)), motion.Length);
            }
        }
        _scout = scout; return scout.Found;
    }

    /// <summary>Contact in a window that nobody watches over.</summary>
    private void CollideInWindow(NBodyWindow window, in BodyImpactEventArgs hit)
    {
        DeferScenarioNotifications();
        try { var tx = BeginTransaction(); var plan = StageCollision(tx, hit, MasterSeed ^ (ulong)_clock.TickCount, CollisionDebris); ResolveWindow(window, tx); FinishCollision(plan); }
        finally { FlushScenarioNotifications(); }
    }

    /// <summary>The end of such a window: the two have parted, and each goes round whatever holds it now. One that nothing holds is gone.</summary>
    private void PartWindow(NBodyWindow window)
    {
        var smallest = window.Bodies.OrderBy(b => b.GravitationalParameter).First(); DeferScenarioNotifications();
        try
        {
            try { ResolveWindow(window); return; } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            var tx = BeginTransaction(); foreach (var field in _debrisFields) if (ReferenceEquals(field.Parent, smallest)) tx.RemoveDebrisField(field);
            Remove(smallest); ResolveWindow(window, tx);
            void Remove(CelestialBody body) { foreach (var moon in body.Children) if (!window.Contains(moon)) Remove(moon); tx.RemoveBody(body); }
        }
        finally { FlushScenarioNotifications(); }
    }

    internal void RestoreCollisions(WorldCollision[]? saved)
    {
        foreach (var c in saved ?? [])
        {
            if (c is null || !Enum.IsDefined(c.Kind) || c.Tick < 0 || c.Tick > _clock.TickCount || new[] { c.Site, c.FarSite, c.Normal, c.Motion }.Any(v => v is not { Length: 3 } || v.Any(n => !double.IsFinite(n))) || string.IsNullOrEmpty(c.Larger) || string.IsNullOrEmpty(c.Smaller) || !(c.OldRadius > 0))
                throw new InvalidDataException("collision-invalid-save: a collision that cannot have happened.");
            _collisions.Add(c); if (c.NewGround) Remake(c.Larger); if (c.FarNewGround) Remake(c.Smaller);
        }
        if (_collisions.Count > MostCollisions) throw new InvalidDataException("collision-invalid-save: too many collisions.");
        void Remake(string name) { foreach (var body in _system.Bodies) if (body.Name == name) body.Remade = true; }
    }
}
