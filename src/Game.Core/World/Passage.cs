using System;
using Engine.Sim;

namespace Game.Core.World;

/// <summary>Things that come by once: a comet, a stray, the Visitor. There is no orbit to wait in and hardly ever a way to stop there,
/// so a trip to one is a matter of being in the right place when it passes.</summary>
public static class Passage
{
    /// <summary>Orbits longer and thinner than this are treated as a single pass.</summary>
    private const double Thin = .6;
    /// <summary>How far ahead a path is followed, seconds. Longer than any flight is worth waiting for.</summary>
    private const double Horizon = 1e8;

    public static bool IsPassing(CelestialBody body)
    { ArgumentNullException.ThrowIfNull(body); return !body.IsCentre && body.Parent!.IsCentre && body.Orbit is { Eccentricity: > Thin }; }

    /// <summary>What it is called in a sentence. Things that only come by have an article; worlds have a name.</summary>
    public static string The(CelestialBody body, bool first = false) => (IsPassing(body) ? first ? "The " : "the " : "") + body.Name;

    /// <summary>A distance at which to let it pass: well inside its pull, and with room to spare.</summary>
    public static double Altitude(CelestialBody body)
    { ArgumentNullException.ThrowIfNull(body); return Math.Max(TransferPlanner.PassingAltitude(body), .4 * body.SoiRadius - body.Radius); }

    /// <summary>The next time its path leads into another world's reach. From then on both are pulled off the orbits they are on now, and
    /// nothing that was worked out before holds.</summary>
    /// <returns>Null when nothing is in its way for as far as it is worth looking.</returns>
    public static (CelestialBody World, double Seconds)? NextMeeting(CelestialBody body, double from)
    {
        ArgumentNullException.ThrowIfNull(body); if (body.Parent is not { } centre) return null;
        double least = from + Horizon; CelestialBody? met = null;
        foreach (var other in centre.Children)
        {
            if (other == body || IsPassing(other)) continue;
            for (double t = from; t < least;)
            {
                var a = body.ParentRelativeState(t); var b = other.ParentRelativeState(t); double room = (a.Position - b.Position).Length - other.SoiRadius;
                if (room <= 0) { least = t; met = other; break; }
                // It picks up speed on the way in, so only a part of the way is taken at once.
                t += Math.Max(60, .3 * room / Math.Max(1, (a.Velocity - b.Velocity).Length));
            }
        }
        return met is null ? null : (met, least);
    }
}
