using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>Finds the push that makes one world run into another at a chosen time.</summary>
/// <param name="AfterSeconds">From now until they touch.</param>
/// <param name="ImpactParameter">Sine of the angle at which they meet: 0 head on, 1 a touch.</param>
internal readonly record struct CollisionCourse(double AfterSeconds, double ImpactParameter)
{
    /// <summary>New motion of <paramref name="body"/>, in the frame of the root.</summary>
    /// <param name="rehearse">Where the body, sent like this, and its target are at a later time, with everything that pulls on them.</param>
    internal OrbitalState Aim(CelestialBody body, CelestialBody at, double time, Func<OrbitalState, double, OrbitalState> rehearse)
    {
        if (ReferenceEquals(body.Parent, at)) return Fall(body, at, time);
        if (body.Parent is not null && ReferenceEquals(body.Parent, at.Parent)) return Cross(body, at, time, rehearse);
        throw new InvalidOperationException($"collision-no-course: {body.Name} can only be sent into the world it goes round, or into another that goes round the same one.");
    }

    /// <summary>A moon coming down: the fall of two bodies towards each other, solved for its energy.</summary>
    private OrbitalState Fall(CelestialBody body, CelestialBody at, double time)
    {
        OrbitalState now = body.ParentRelativeState(time), centre = at.AbsoluteState(time); double from = now.Position.Length, touch = body.Radius + at.Radius, mu = body.GravitationalParameter + at.GravitationalParameter;
        double b = ImpactParameter, wanted = AfterSeconds; if (from <= touch * 1.01) throw new InvalidOperationException("collision-no-course: they already touch.");
        // With less energy than this it would never have been out here.
        double least = mu * (b * b * touch / (from * from) - 1 / from) / (1 - b * b * touch * touch / (from * from)); least += Math.Abs(least) * 1e-12;
        double Swing(double energy) => b * touch * Math.Sqrt(2 * (energy + mu / touch));
        double longest = Seconds(least, false); bool rising = wanted > longest; double low = least, high = rising ? -1e-9 * mu / from : mu / touch;
        if (!rising) while (Seconds(high, false) > wanted) { high *= 4; if (high > 1e6 * mu / touch) throw new InvalidOperationException("collision-no-course: not in so short a time."); }
        else if (Seconds(high, true) < wanted) throw new InvalidOperationException("collision-no-course: not after so long a time.");
        for (int i = 0; i < 200 && high - low > 1e-15 * mu / touch; i++) { double middle = low + (high - low) / 2; if (Seconds(middle, rising) > wanted != rising) low = middle; else high = middle; }
        double e = low + (high - low) / 2, h = Swing(e), inward = Math.Sqrt(Math.Max(0, 2 * (e + mu / from) - h * h / (from * from)));
        Vec3d radial = now.Position / from, along = now.Velocity - radial * Vec3d.Dot(now.Velocity, radial); along = along.LengthSquared > 0 ? along.Normalized() : Vec3d.Cross(Math.Abs(radial.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX, radial).Normalized();
        return new(centre.Position + now.Position, centre.Velocity + radial * (rising ? inward : -inward) + along * (h / from));

        double Seconds(double energy, bool outward)
        {
            double swing = Swing(energy), a = -mu / (2 * energy), e2 = Math.Sqrt(Math.Max(0, 1 + 2 * energy * swing * swing / (mu * mu))), rate = Math.Sqrt(mu / Math.Abs(a * a * a));
            double Mean(double r)
            {
                if (energy > 0) { double f = Math.Acosh(Math.Max(1, (1 - r / a) / e2)); return e2 * Math.Sinh(f) - f; }
                double anomaly = Math.Acos(Math.Clamp((1 - r / a) / e2, -1, 1)); return anomaly - e2 * Math.Sin(anomaly);
            }
            return energy > 0 ? (Mean(from) - Mean(touch)) / rate : ((outward ? 2 * Math.PI - Mean(from) : Mean(from)) - Mean(touch)) / rate;
        }
    }

    /// <summary>One moon of a planet sent after another: Lambert's problem, aimed beside the other by as much as their pull will bend it back.</summary>
    private OrbitalState Cross(CelestialBody body, CelestialBody at, double time, Func<OrbitalState, double, OrbitalState> rehearse)
    {
        var parent = body.Parent!; OrbitalState now = body.ParentRelativeState(time), there = at.ParentRelativeState(time), centre = parent.AbsoluteState(time);
        // In the window everything pulls on everything, so a moon and its planet go round each other a little faster than the moon does on rails.
        double mu = parent.GravitationalParameter + body.GravitationalParameter, muThere = parent.GravitationalParameter + at.GravitationalParameter;
        OrbitalState meeting = OrbitalMechanics.ToStateVectors(OrbitalMechanics.FromStateVectors(there.Position, there.Velocity, muThere, time), time + AfterSeconds);
        Vec3d normal = Vec3d.Cross(now.Position, now.Velocity).Normalized(), aim = meeting.Position; double touch = body.Radius + at.Radius, pull = 2 * (body.GravitationalParameter + at.GravitationalParameter) / touch;
        for (int i = 0; ; i++)
        {
            if (Lambert.Solve(now.Position, aim, AfterSeconds, mu, normal) is not { } way) throw new InvalidOperationException("collision-no-course: there is no way there in that time.");
            var sent = new OrbitalState(centre.Position + now.Position, centre.Velocity + way.Departure); double far = Math.Max((way.Arrival - meeting.Velocity).Length, 1e-3);
            if (i == Tries)
            {
                if (Below(OrbitalMechanics.FromStateVectors(now.Position, way.Departure, mu, time)) < parent.ClearRadius + body.Radius) throw new InvalidOperationException($"collision-no-course: the way there leads through {parent.Name}.");
                return sent;
            }
            // Looked at a little before they meet, and closer once the way is nearly right. From there on it is only the two of them, and their swing about each other says how they will touch.
            double early = Math.Min((i < 4 ? 12 : 2.5) * touch / far, .1 * AfterSeconds); OrbitalState seen = rehearse(sent, time + AfterSeconds - early); Vec3d closing = seen.Velocity; double speed2 = Math.Max(closing.LengthSquared, 1e-6), speed = Math.Sqrt(speed2);
            Vec3d flat = normal - closing * (Vec3d.Dot(normal, closing) / speed2), wanted = flat.Normalized() * (-ImpactParameter * touch * Math.Sqrt(Math.Max(0, speed2 + pull * (1 - touch / seen.Position.Length))));
            aim += Vec3d.Cross(closing, wanted - Vec3d.Cross(seen.Position, closing)) / speed2 - closing / speed * (speed * early + Vec3d.Dot(seen.Position, closing) / speed);
        }
    }
    /// <summary>Rounds of aiming. Each finds nearly all of what the one before left.</summary>
    private const int Tries = 8;

    /// <summary>How low a way leads, if its lowest point is passed on it.</summary>
    private double Below(in OrbitalElements orbit)
    {
        double turn = 2 * Math.PI / Math.Sqrt(orbit.GravitationalParameter / Math.Abs(Math.Pow(orbit.SemiMajorAxis, 3))), start = orbit.MeanAnomalyAtEpoch;
        double passes = orbit.Eccentricity < 1 ? (Math.IEEERemainder(start, 2 * Math.PI) is var m && m < 0 ? -m : 2 * Math.PI - m) / (2 * Math.PI) * turn : start < 0 ? -start / (2 * Math.PI) * turn : double.PositiveInfinity;
        return passes < AfterSeconds ? orbit.PeriapsisRadius : double.PositiveInfinity;
    }
}
