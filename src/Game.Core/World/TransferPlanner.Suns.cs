using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.World;

// From one of a pair to the other: two suns that go round each other.
public static partial class TransferPlanner
{
    /// <summary>One of two that go round each other. Such a one holds sway over a good part of the way to the other, so a path towards it cannot be
    /// told from the pull of both in the middle alone.</summary>
    private static bool OfPair(CelestialBody body) => body.Parent is { IsBarycentre: true } point && point.Children.Take(2).Contains(body);
    /// <summary>True for the two that go round each other. They always stand on opposite sides of the point between them, so no date is better
    /// than another.</summary>
    internal static bool Facing(CelestialBody from, CelestialBody to) => from != to && from.Parent == to.Parent && OfPair(from) && OfPair(to);

    /// <summary>Time between the edge of a sun's reach and the sun, straight up or down, for a speed at the edge.</summary>
    private static double Climb(CelestialBody sun, double speed)
    {
        const int parts = 32; double edge = sun.SoiRadius, time = 0;
        for (int i = 0; i < parts; i++) { double r = edge * (i + .5) / parts; time += edge / parts / Math.Sqrt(speed * speed + 2 * sun.GravitationalParameter * (1 / r - 1 / edge)); }
        return time;
    }

    /// <summary>The speed at the edge with which a stretch in the open and the way between the edge and the sun take so long together.</summary>
    private static double Pace(CelestialBody sun, double open, double time)
    {
        double slow = 1, fast = 1e7; for (int i = 0; i < 60; i++) { double middle = Math.Sqrt(slow * fast); if (Climb(sun, middle) + open / middle > time) slow = middle; else fast = middle; }
        return Math.Sqrt(slow * fast);
    }

    /// <summary>The path from a place in the open to one of a pair: to the edge of its reach under the pull of both, and from there down to it.</summary>
    /// <param name="low">Wanted lowest point, from its centre, passed on the side that goes round eastwards.</param>
    /// <returns>Velocity at the start, and velocity against the sun at the edge of its reach.</returns>
    private static (Vec3d Departure, Vec3d Arrival)? Into(CelestialBody sun, in Vec3d from, double leaves, double arrives, double low)
    {
        double mu = sun.GravitationalParameter, edge = sun.SoiRadius; Vec3d way = sun.ParentRelativeState(arrives).Position - from; double open = Math.Max(.02 * edge, way.Length - edge);
        Vec3d speed = way.Normalized() * Pace(sun, open, arrives - leaves);
        for (int round = 0; round < 80; round++)
        {
            double v = speed.Length, at = arrives - Climb(sun, v); if (v > 1e6) return null; if (at - leaves < 60) { speed *= 1.1; continue; }
            // How far to the side of the sun to steer, so that its pull bends the path to the wanted height.
            way = speed / v; double beside = Math.Min(.9 * edge, low * Math.Sqrt(Math.Max(0, v * v + 2 * mu * (1 / low - 1 / edge))) / v); Vec3d side = Vec3d.Cross(way, Vec3d.UnitY); if (side.Length < 1e-9) return null;
            var there = sun.ParentRelativeState(at); Vec3d place = there.Position - way * Math.Sqrt(edge * edge - beside * beside) + side.Normalized() * beside;
            // Nearly straight outwards, so the side on which the path bends says nothing: it always takes the short way.
            if (Lambert.Solve(from, place, at - leaves, sun.Parent!.GravitationalParameter, Vec3d.Cross(from, place)) is not { } path) return null;
            // A little faster means a good deal more time for the stretch in the open, which then asks for less. The longer the way inside, the more so.
            Vec3d change = path.Arrival - there.Velocity - speed; if (change.Length < .01) return (path.Departure, path.Arrival - there.Velocity); speed += Held(change / (1 + edge / open), v);
        }
        return null;
    }
    private static Vec3d Held(in Vec3d change, double speed) => change.Length > .3 * speed ? change * (.3 * speed / change.Length) : change;

    /// <summary>Speeds for a flight between two suns, at the edges of what they hold: against the first on leaving it, and against the second.</summary>
    private static (Vec3d Out, Vec3d In)? Crossing(CelestialBody from, CelestialBody to, double leave, double flight)
    {
        double edge = from.SoiRadius; Vec3d way = to.ParentRelativeState(leave + flight).Position - from.ParentRelativeState(leave).Position; double open = Math.Max(.1 * edge, way.Length - edge); Vec3d speed = way.Normalized() * Pace(from, open, flight);
        for (int round = 0; round < 80; round++)
        {
            double v = speed.Length, away = leave + Climb(from, v); if (v > 1e6) return null; if (away - leave > .98 * flight) { speed *= 1.1; continue; }
            var start = from.ParentRelativeState(away); if (Into(to, start.Position + speed / v * edge, away, leave + flight, to.Radius * 3) is not { } path) return null;
            Vec3d change = path.Departure - start.Velocity - speed; if (change.Length < .02) return (speed, path.Arrival); speed += Held(change / (1 + edge / open), v);
        }
        return null;
    }

    /// <summary>Three ways across: the cheapest that is not endlessly slow, and two that cost more and take less time.</summary>
    private static DepartureCalendar Crossings(CelestialBody from, CelestialBody to, double now, double? parkingRadius, Vec3d? parkingNormal)
    {
        double apart = from.Orbit!.Value.SemiMajorAxis + to.Orbit!.Value.SemiMajorAxis, typical = Math.PI * Math.Sqrt(Math.Pow(apart / 2, 3) / from.Parent!.GravitationalParameter), least = double.PositiveInfinity, best = 0;
        double hold = 2 * from.GravitationalParameter / from.SoiRadius;
        for (int i = 0; i <= 60; i++)
        {
            double flight = typical * .1 * Math.Pow(15, i / 60.0); if (Crossing(from, to, now, flight) is not { } x) continue;
            // Whatever leaves at all still has some speed at the edge, so asking for less saves nothing.
            double cost = Math.Sqrt(Math.Max(hold * 1.2, x.Out.LengthSquared)) * (1 + .15 * flight / typical) + .3 * x.In.Length; if (cost < least) (least, best) = (cost, flight);
        }
        var windows = new List<TransferWindow>(); foreach (double share in (double[])[1, .75, .55]) if (best > 0 && Describe(from, to, now, best * share, parkingRadius, parkingNormal) is { } window) windows.Add(window);
        return new(windows, []);
    }
}
